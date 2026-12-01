using System.IO;

namespace TypeOver;

// Diagnostic log of touchpad input, enabled only by launching TypeOver with
// --trace-touchpad. Writes to %TEMP%\TypeOver-touchpad-trace.log.
static class TouchpadTrace
{
    static readonly object Gate = new();
    static readonly StreamWriter? Writer = Open();

    public static bool Enabled => Writer is not null;
    public static string FilePath => Path.Combine(Path.GetTempPath(), "TypeOver-touchpad-trace.log");

    static StreamWriter? Open()
    {
        if (!Environment.GetCommandLineArgs().Contains("--trace-touchpad", StringComparer.OrdinalIgnoreCase))
            return null;
        try
        {
            return new StreamWriter(FilePath, append: false) { AutoFlush = true };
        }
        catch (IOException)
        {
            return null;
        }
    }

    public static void Write(long now, string message)
    {
        if (Writer is null)
            return;
        lock (Gate)
            Writer.WriteLine($"{now % 100000,6} {message}");
    }

    public static string Describe(IEnumerable<TouchContact> contacts) =>
        string.Join(" ", contacts.Select(c => $"[{c.Id} {(c.Tip ? "T" : "-")}{(c.Confidence ? "C" : "-")} {c.X},{c.Y}]"));
}
