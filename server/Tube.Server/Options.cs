namespace Tube.Server;

public sealed record Options(int Port, string Lang, string Region, string ClientVersion, string WebDir,
    string? ResolverUrl = null, string? ResolverToken = null,
    string? GoogleClientId = null, string? GoogleClientSecret = null, string DataDir = "data", bool LegacyCookies = false,
    string TvClientVersion = Options.DefaultTvClientVersion)
{
    public const string Version = "0.1.0";

    /// <summary>YouTube's TV client version for saved albums (AlbumLibrary): the one ytmusicapi PR #1039 ran live in Nov 2026. YouTube refuses versions that get too old; override with TUBE_TV_CLIENT_VERSION.</summary>
    public const string DefaultTvClientVersion = "7.20250923.13.00";

    /// <summary>Google sign-in is available: both halves of the OAuth client are set.</summary>
    public bool LoginAvailable => GoogleClientId is not null && GoogleClientSecret is not null;

    public static Options From(IConfiguration c)
    {
        static string S(IConfiguration c, string key, string fallback)
        {
            var v = Get(c, key);
            return string.IsNullOrWhiteSpace(v) ? fallback : v.Trim();
        }
        static string? Opt(IConfiguration c, string key) => S(c, key, "") is var v && v.Length > 0 ? v : null;
        // New settings are read under their TUBE_ name only (no Station / Tunebox fallback).
        static string? New(IConfiguration c, string key) => string.IsNullOrWhiteSpace(c[key]) ? null : c[key]!.Trim();

        var portText = S(c, "TUBE_PORT", "7336");
        if (!int.TryParse(portText, out var port) || port is < 1 or > 65535)
            throw new InvalidOperationException($"TUBE_PORT must be a port number, got \"{portText}\".");

        return new Options(
            port,
            S(c, "TUBE_LANG", "en"),
            // Empty means YouTube picks the region from the server's IP.
            S(c, "TUBE_REGION", ""),
            S(c, "TUBE_CLIENT_VERSION", "1.20251110.01.00"),
            S(c, "TUBE_WEB", Path.Combine(AppContext.BaseDirectory, "web")),
            // Optional yt-resolver sidecar: audio always comes from it (no yt-dlp in this server).
            NormalizeUrl(Get(c, "TUBE_RESOLVER_URL")),
            Opt(c, "TUBE_RESOLVER_TOKEN"),
            // Optional Google sign-in (OAuth client of type "TVs and Limited Input devices").
            New(c, "TUBE_GOOGLE_CLIENT_ID"),
            New(c, "TUBE_GOOGLE_CLIENT_SECRET"),
            // Writable folder for google.json (the refresh token).
            New(c, "TUBE_DATA") ?? Path.Combine(AppContext.BaseDirectory, "data"),
            // The cookies.txt account was replaced by Google sign-in; these are only noticed to say so.
            Opt(c, "TUBE_COOKIES") is not null || Opt(c, "TUBE_RESOLVER_ACCOUNT_TOKEN") is not null,
            New(c, "TUBE_TV_CLIENT_VERSION") ?? DefaultTvClientVersion);
    }

    /// <summary>
    /// Deprecated names, to be dropped later: the app was called Station (until 0.1.0) and Tunebox before that.
    /// When TUBE_X is unset, STATION_X is read, then TUNEBOX_X.
    /// </summary>
    internal static string? Get(IConfiguration c, string key)
    {
        var rest = key["TUBE_".Length..];
        foreach (var name in new[] { key, "STATION_" + rest, "TUNEBOX_" + rest })
            if (!string.IsNullOrWhiteSpace(c[name])) return c[name];
        return null;
    }

    static string? NormalizeUrl(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return null;
        v = v.Trim().TrimEnd('/');
        if (!Uri.TryCreate(v, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
            throw new InvalidOperationException($"TUBE_RESOLVER_URL must be an http(s) URL, got \"{v}\".");
        return v;
    }
}
