using System.Diagnostics;

namespace Tube.Windows;

/// <summary>
/// Starts the bundled tube-server.exe (server\ next to Tube.exe) when no other server is
/// configured, and stops it when the app exits. If a Tube server already answers on the port
/// (started by hand, or a second Tube window), that one is used instead.
/// </summary>
public sealed class ServerHost : IDisposable
{
    readonly Settings settings;
    Process? process;
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(2) };

    public ServerHost(Settings settings) => this.settings = settings;

    public string Url => settings.Server.Length > 0 ? settings.Server.TrimEnd('/') : $"http://localhost:{settings.Port}";

    public string? Log { get; private set; }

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

    /// <summary>Makes sure a server answers at <see cref="Url"/>. Returns an error to show, or null.</summary>
    public async Task<string?> Ensure()
    {
        if (await Answers(Url)) return null;
        if (settings.Server.Length > 0) return $"The Tube server at {Url} does not answer.";

        var exe = Path.Combine(Settings.Dir, "server", "tube-server.exe");
        if (!File.Exists(exe)) return $"The bundled server is missing ({exe}).";

        if (process is null || process.HasExited)
        {
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(exe)!,
            };
            psi.Environment["TUBE_PORT"] = settings.Port.ToString();
            psi.Environment["TUBE_WEB"] = Path.Combine(Settings.Dir, "web");
            var ytdlp = settings.YtDlp.Length > 0 ? settings.YtDlp : Path.Combine(Settings.Dir, "yt-dlp.exe");
            if (settings.YtDlp.Length > 0 || File.Exists(ytdlp)) psi.Environment["TUBE_YTDLP"] = ytdlp;
            if (settings.Cookies.Length > 0) psi.Environment["TUBE_COOKIES"] = settings.Cookies;
            try
            {
                process = Process.Start(psi);
            }
            catch (Exception e)
            {
                return "Could not start the bundled server: " + e.Message;
            }
            if (process is null) return "Could not start the bundled server.";
            var log = new System.Text.StringBuilder();
            process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (log) { log.AppendLine(e.Data); Log = log.ToString(); } };
            process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (log) { log.AppendLine(e.Data); Log = log.ToString(); } };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }

        // Native AOT starts in well under a second; allow slack for a cold disk, an antivirus scan
        // of a freshly installed exe, or the first-run firewall prompt.
        for (var i = 0; i < 150; i++)
        {
            if (await Answers(Url)) return null;
            if (process.HasExited) return "The bundled server stopped right away.\n\n" + (Log ?? "");
            await Task.Delay(200);
        }
        return "The bundled server did not start in time.\n\n" + (Log ?? "");
    }

    public void Dispose()
    {
        try
        {
            if (process is { HasExited: false }) process.Kill(true);
        }
        catch { /* already gone */ }
        process?.Dispose();
    }
}
