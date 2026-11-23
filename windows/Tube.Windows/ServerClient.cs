namespace Tube.Windows;

/// <summary>
/// The app is a thin client: the Tube server runs only as the Docker container (default
/// http://localhost:7336). This checks that it answers; nothing is started from here.
/// </summary>
public sealed class ServerClient
{
    public const string DefaultUrl = "http://localhost:7336";

    readonly Settings settings;
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };

    public ServerClient(Settings settings) => this.settings = settings;

    public string Url => settings.Server.Length > 0 ? settings.Server.TrimEnd('/') : DefaultUrl;

    static async Task<bool> Answers(string url)
    {
        try
        {
            var body = await Http.GetStringAsync(url + "/api/info");
            // "station" and "tunebox" are former names (deprecated), so an older server still counts.
            return body.Contains("\"tube\"", StringComparison.Ordinal) || body.Contains("\"station\"", StringComparison.Ordinal)
                || body.Contains("\"tunebox\"", StringComparison.Ordinal);
        }
        catch { return false; }
    }

    /// <summary>Checks that a server answers at <see cref="Url"/>. Returns an error to show, or null.</summary>
    public async Task<string?> Ensure()
    {
        if (await Answers(Url)) return null;
        return $"No Tube server answers at {Url}.\n\n"
            + "The server runs only as the Docker container: start Docker Desktop and the tube container "
            + "(docker compose up -d in the personal-arr repo), or set \"server\" in tube.json to its address. Then press Retry.";
    }
}
