using System.Diagnostics;
using System.Globalization;

namespace Station.Server;

public sealed record AudioSource(string Url, string MimeType, DateTimeOffset Expires);

/// <summary>Thrown when no playable audio could be found for a track.</summary>
public sealed class ResolveException(string message) : Exception(message);

public interface IResolver
{
    Task<AudioSource> Resolve(string videoId, bool low = false);
    void Forget(string videoId, bool low = false);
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
    // Tracks whose URL was refused once: the next resolve uses yt-dlp's plain defaults instead.
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> fallback = new();

    // m4a (AAC) first: every target plays it, including Chromium 56 on Tizen 5.0. Opus/WebM is a last resort.
    const string Format = "bestaudio[ext=m4a]/bestaudio[acodec^=mp4a]/bestaudio";
    // Low consumption: the smallest AAC (itag 139, about 48 kbps).
    const string LowFormat = "bestaudio[ext=m4a][abr<=64]/worstaudio[ext=m4a]/worstaudio";

    // The cache and the "refused once" set are keyed by track and quality, so low and normal never mix.
    internal static string Key(string videoId, bool low) => low ? videoId + "|low" : videoId;

    public Task<AudioSource> Resolve(string videoId, bool low = false) => cache.Get(Key(videoId, low), () => Run(videoId, low), src =>
    {
        var left = src.Expires - DateTimeOffset.UtcNow - TimeSpan.FromMinutes(10);
        return left > TimeSpan.Zero ? left : TimeSpan.FromMinutes(1);
    });

    public void Forget(string videoId, bool low = false)
    {
        cache.Forget(Key(videoId, low));
        fallback[Key(videoId, low)] = true;
    }

    /// <summary>
    /// The yt-dlp arguments for one attempt. With a JavaScript runtime (Deno) installed, yt-dlp
    /// prefers YouTube's TV clients, and on 2026-11-18 their audio URLs were refused (403) to anyone
    /// but yt-dlp's own downloader. The other default clients give URLs that play from any HTTP
    /// client, so the TV ones are left out unless a URL was refused once.
    /// </summary>
    internal static List<string> Args(string videoId, string clients, bool plainDefaults, bool low = false)
    {
        var args = new List<string> { "-f", low ? LowFormat : Format, "--no-playlist", "--no-warnings", "--quiet" };
        if (!plainDefaults && clients.Length > 0) { args.Add("--extractor-args"); args.Add("youtube:player_client=" + clients); }
        args.AddRange(["--print", "url", "--print", "ext", "--", "https://music.youtube.com/watch?v=" + videoId]);
        return args;
    }

    async Task<AudioSource> Run(string videoId, bool low)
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
            foreach (var a in Args(videoId, opts.YtDlpClients, fallback.TryRemove(Key(videoId, low), out _), low)) psi.ArgumentList.Add(a);

            Process p;
            try { p = Process.Start(psi) ?? throw new ResolveException("could not start yt-dlp"); }
            catch (System.ComponentModel.Win32Exception)
            {
                throw new ResolveException($"yt-dlp was not found (\"{opts.YtDlp}\"). Install it or set STATION_YTDLP.");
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
