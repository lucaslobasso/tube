using System.Diagnostics;
using System.Globalization;

namespace Tunebox.Server;

public sealed record AudioSource(string Url, string MimeType, DateTimeOffset Expires);

/// <summary>Thrown when no playable audio could be found for a track.</summary>
public sealed class ResolveException(string message) : Exception(message);

public interface IResolver
{
    Task<AudioSource> Resolve(string videoId);
    void Forget(string videoId);
}

/// <summary>
/// Finds a track's audio URL with yt-dlp. YouTube changes how stream URLs are protected every few
/// weeks (signatures, "n" throttling, PO tokens); yt-dlp keeps up with that, so this server does
/// not try to. Results are cached until shortly before the URL expires.
/// </summary>
public sealed class Resolver(Options opts) : IResolver
{
    readonly TtlCache<AudioSource> cache = new(2000);
    readonly SemaphoreSlim slots = new(4);

    // m4a (AAC) first: every target plays it, including Chromium 56 on Tizen 5.0. Opus/WebM is a last resort.
    const string Format = "bestaudio[ext=m4a]/bestaudio[acodec^=mp4a]/bestaudio";

    public Task<AudioSource> Resolve(string videoId) => cache.Get(videoId, () => Run(videoId), src =>
    {
        var left = src.Expires - DateTimeOffset.UtcNow - TimeSpan.FromMinutes(10);
        return left > TimeSpan.Zero ? left : TimeSpan.FromMinutes(1);
    });

    public void Forget(string videoId) => cache.Forget(videoId);

    async Task<AudioSource> Run(string videoId)
    {
        await slots.WaitAsync();
        try
        {
            var psi = new ProcessStartInfo(opts.YtDlp)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in new[]
            {
                "-f", Format, "--no-playlist", "--no-warnings", "--quiet",
                "--print", "url", "--print", "ext",
                "--", "https://music.youtube.com/watch?v=" + videoId,
            }) psi.ArgumentList.Add(a);

            Process p;
            try { p = Process.Start(psi) ?? throw new ResolveException("could not start yt-dlp"); }
            catch (System.ComponentModel.Win32Exception)
            {
                throw new ResolveException($"yt-dlp was not found (\"{opts.YtDlp}\"). Install it or set TUNEBOX_YTDLP.");
            }
            using (p)
            {
                var outTask = p.StandardOutput.ReadToEndAsync();
                var errTask = p.StandardError.ReadToEndAsync();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
                try { await p.WaitForExitAsync(timeout.Token); }
                catch (OperationCanceledException)
                {
                    try { p.Kill(true); } catch { /* already gone */ }
                    throw new ResolveException("yt-dlp timed out");
                }
                var lines = (await outTask).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var err = (await errTask).Trim();
                if (p.ExitCode != 0 || lines.Length < 2)
                    throw new ResolveException(err.Length > 0 ? FirstLine(err) : $"yt-dlp exited with {p.ExitCode}");
                return Source(lines[0], lines[1]);
            }
        }
        finally { slots.Release(); }
    }

    internal static AudioSource Source(string url, string ext)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !IsYouTubeMedia(uri.Host))
            throw new ResolveException("yt-dlp returned an unexpected URL");
        var mime = ext switch { "m4a" or "mp4" => "audio/mp4", "webm" => "audio/webm", "mp3" => "audio/mpeg", _ => "application/octet-stream" };
        // googlevideo URLs carry their own expiry as a unix timestamp.
        var expires = DateTimeOffset.UtcNow.AddHours(5);
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        if (long.TryParse(query["expire"], NumberStyles.None, CultureInfo.InvariantCulture, out var unix))
            expires = DateTimeOffset.FromUnixTimeSeconds(unix);
        return new AudioSource(url, mime, expires);
    }

    /// <summary>The proxy only ever fetches from YouTube's media hosts.</summary>
    internal static bool IsYouTubeMedia(string host) =>
        host.EndsWith(".googlevideo.com", StringComparison.OrdinalIgnoreCase);

    static string FirstLine(string s)
    {
        var line = s.Split('\n')[0].Trim();
        return line.Length > 300 ? line[..300] : line;
    }

    /// <summary>True when the configured yt-dlp can be started. Checked once at startup for the log and /api/info.</summary>
    public static async Task<string?> Version(string ytdlp)
    {
        try
        {
            var psi = new ProcessStartInfo(ytdlp) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add("--version");
            using var p = Process.Start(psi);
            if (p is null) return null;
            var output = await p.StandardOutput.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await p.WaitForExitAsync(timeout.Token);
            return p.ExitCode == 0 ? output.Trim() : null;
        }
        catch { return null; }
    }
}
