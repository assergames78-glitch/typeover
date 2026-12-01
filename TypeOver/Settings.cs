using System.IO;
using System.Text.Json;

namespace TypeOver;

sealed record Settings
{
    public const double MinSpeed = 0.25;
    public const double MaxSpeed = 4;

    public double PointerSpeed { get; init; } = 1;
    public double ScrollSpeed { get; init; } = 1;
    public bool InvertScroll { get; init; }
    public bool TrackpadEnabled { get; init; } = true;
    // Send the laptop touchpad as a real multitouch trackpad (iPadOS 14.5+)
    // rather than as a mouse.
    public bool TrackpadGestures { get; init; } = true;
    // Ctrl sends Command and the Windows key sends Control.
    public bool CtrlAsCommand { get; init; } = true;
    // Double-tap and hold on the touchpad to drag (trackpad mode).
    public bool TapToDrag { get; init; } = true;
    public bool ReverseTrackpadX { get; init; }
    public bool ReverseTrackpadY { get; init; }

    public Settings Normalized() => this with
    {
        PointerSpeed = Clamp(PointerSpeed),
        ScrollSpeed = Clamp(ScrollSpeed)
    };

    static double Clamp(double value) =>
        double.IsFinite(value) ? Math.Clamp(value, MinSpeed, MaxSpeed) : 1;
}

// Reads and writes settings.json in %APPDATA%\TypeOver. A missing or corrupt
// file falls back to defaults; failures to save are ignored.
sealed class SettingsStore(string path)
{
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "TypeOver", "settings.json");

    public string FilePath { get; } = path;

    public Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return (JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Options) ?? new()).Normalized();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
        }
        return new();
    }

    public bool Save(Settings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var temporary = FilePath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings.Normalized(), Options));
            File.Move(temporary, FilePath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
