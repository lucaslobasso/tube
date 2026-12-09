using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tube.Windows;

/// <summary>
/// tube.json next to Tube.exe. Every field is optional.
/// </summary>
public sealed class Settings
{
    /// <summary>Address of the Tube server (the Docker container). Empty: http://localhost:7336.</summary>
    public string Server { get; set; } = "";

    /// <summary>Closing the window hides it to the tray and the music keeps playing.</summary>
    public bool CloseToTray { get; set; }

    /// <summary>Low consumption mode: lower audio quality, smaller artwork, no preloading, less memory while hidden. Toggled from the tray, Settings or this file (watched).</summary>
    public bool LowConsumption { get; set; }

    /// <summary>PIN gate (transit-ui 0.5.0): the server's TRANSIT_DEVICE_KEY. Sent as X-Transit-Device to the server origin only, so this app skips the PIN. Empty: no header (the page shows the PIN gate when the server has one).</summary>
    public string DeviceKey { get; set; } = "";

    /// <summary>Discord Rich Presence: the Application ID (public, not a secret) of a Discord application named Tube. Empty: off. Read at start, so changing it needs a Tube restart.</summary>
    public string? DiscordClientId { get; set; } = "";

    public static string Dir => AppContext.BaseDirectory;

    public static string FilePath => Path.Combine(Dir, "tube.json");

    /// <summary>
    /// Reads tube.json without any UI. Null when it cannot be read right now (being written, bad JSON),
    /// so a caller can retry. A missing file is the defaults.
    /// </summary>
    public static Settings? TryRead()
    {
        try
        {
            if (!File.Exists(FilePath)) return new Settings();
            using var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs);
            return JsonSerializer.Deserialize(sr.ReadToEnd(), AppJson.Default.Settings) ?? new Settings();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    static readonly System.Text.RegularExpressions.Regex LowKey =
        new("(\"lowConsumption\"\\s*:\\s*)(true|false)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    static readonly System.Text.RegularExpressions.Regex OpenBrace =
        new("^[ \\t]*\\{", System.Text.RegularExpressions.RegexOptions.Multiline);

    /// <summary>
    /// Writes "lowConsumption" into tube.json as a text edit, so every other key and the comments stay as they are.
    /// Returns false when the file could not be written.
    /// </summary>
    public static bool WriteLow(bool on)
    {
        var value = on ? "true" : "false";
        try
        {
            var text = File.Exists(FilePath) ? File.ReadAllText(FilePath) : "{\n}\n";
            if (LowKey.IsMatch(text)) text = LowKey.Replace(text, "${1}" + value, 1);
            else if (OpenBrace.IsMatch(text)) text = OpenBrace.Replace(text, m => m.Value + "\n  \"lowConsumption\": " + value + ",", 1);
            else text = "{\n  \"lowConsumption\": " + value + "\n}\n";
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, text);
            File.Move(tmp, FilePath, true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public static Settings Load()
    {
        var path = Path.Combine(Dir, "tube.json");
        // Deprecated: the app was called Station, and Tunebox before that. Adopt the old settings file
        // (rename; read in place if that fails).
        foreach (var name in new[] { "station.json", "tunebox.json" })
        {
            var old = Path.Combine(Dir, name);
            if (File.Exists(path) || !File.Exists(old)) continue;
            try { File.Move(old, path); } catch { path = old; }
            break;
        }
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize(File.ReadAllText(path), AppJson.Default.Settings) ?? new Settings();
        }
        catch (JsonException e)
        {
            MessageBox.Show($"tube.json could not be read, using defaults.\n\n{e.Message}", "Tube", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        return new Settings();
    }
}

/// <summary>Window placement, remembered per user.</summary>
public sealed class Placement
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Maximized { get; set; }

    static string File => Path.Combine(Program.DataDir, "window.json");

    public static Placement? Load()
    {
        try { return System.IO.File.Exists(File) ? JsonSerializer.Deserialize(System.IO.File.ReadAllText(File), AppJson.Default.Placement) : null; }
        catch { return null; }
    }

    public void Save()
    {
        try { System.IO.File.WriteAllText(File, JsonSerializer.Serialize(this, AppJson.Default.Placement)); }
        catch { /* not fatal */ }
    }
}

/// <summary>A message from the page: the player's state, for the tray.</summary>
public sealed class PageState
{
    public string Type { get; set; } = "";
    public bool Playing { get; set; }
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string? Album { get; set; }

    /// <summary>The track's own Google image URL (never the local /api/img one).</summary>
    public string? Thumb { get; set; }

    /// <summary>Seconds into the track and its length (0 when unknown); the page sends them with every state.</summary>
    public double Position { get; set; }
    public double Duration { get; set; }

    /// <summary>Waiting for audio: between tracks or buffering.</summary>
    public bool Loading { get; set; }

    /// <summary>For type "low": the page's low consumption setting.</summary>
    public bool Low { get; set; }
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(Settings))]
[JsonSerializable(typeof(Placement))]
[JsonSerializable(typeof(PageState))]
internal partial class AppJson : JsonSerializerContext;
