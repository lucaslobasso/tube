using System.Text.Json;
using System.Text.Json.Serialization;

namespace Station.Windows;

/// <summary>
/// station.json next to Station.exe. Every field is optional.
/// </summary>
public sealed class Settings
{
    /// <summary>A Station server elsewhere (e.g. "http://192.168.1.20:7336"). Empty: start the bundled one.</summary>
    public string Server { get; set; } = "";

    /// <summary>Port of the bundled server.</summary>
    public int Port { get; set; } = 7336;

    /// <summary>Path to yt-dlp for the bundled server. Empty: yt-dlp.exe next to Station.exe, else PATH.</summary>
    public string YtDlp { get; set; } = "";

    /// <summary>Closing the window hides it to the tray and the music keeps playing.</summary>
    public bool CloseToTray { get; set; }

    public static string Dir => AppContext.BaseDirectory;

    public static Settings Load()
    {
        var path = Path.Combine(Dir, "station.json");
        // The app used to be called Tunebox: adopt its settings file (rename; read in place if that fails).
        var old = Path.Combine(Dir, "tunebox.json");
        if (!File.Exists(path) && File.Exists(old))
        {
            try { File.Move(old, path); } catch { path = old; }
        }
        try
        {
            if (File.Exists(path))
                return JsonSerializer.Deserialize(File.ReadAllText(path), AppJson.Default.Settings) ?? new Settings();
        }
        catch (JsonException e)
        {
            MessageBox.Show($"station.json could not be read, using defaults.\n\n{e.Message}", "Station", MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(Settings))]
[JsonSerializable(typeof(Placement))]
[JsonSerializable(typeof(PageState))]
internal partial class AppJson : JsonSerializerContext;
