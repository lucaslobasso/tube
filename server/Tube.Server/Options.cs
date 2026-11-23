namespace Tube.Server;

public sealed record Options(int Port, string YtDlp, string Lang, string Region, string ClientVersion, string WebDir, string YtDlpClients,
    string? ResolverUrl = null, string? ResolverToken = null, string? Cookies = null, string? ResolverAccountToken = null)
{
    public const string Version = "0.1.0";

    public static Options From(IConfiguration c)
    {
        static string S(IConfiguration c, string key, string fallback)
        {
            var v = Get(c, key);
            return string.IsNullOrWhiteSpace(v) ? fallback : v.Trim();
        }
        static string? Opt(IConfiguration c, string key) => S(c, key, "") is var v && v.Length > 0 ? v : null;

        var portText = S(c, "TUBE_PORT", "7336");
        if (!int.TryParse(portText, out var port) || port is < 1 or > 65535)
            throw new InvalidOperationException($"TUBE_PORT must be a port number, got \"{portText}\".");

        return new Options(
            port,
            S(c, "TUBE_YTDLP", "yt-dlp"),
            S(c, "TUBE_LANG", "en"),
            // Empty means YouTube picks the region from the server's IP.
            S(c, "TUBE_REGION", ""),
            S(c, "TUBE_CLIENT_VERSION", "1.20251110.01.00"),
            S(c, "TUBE_WEB", Path.Combine(AppContext.BaseDirectory, "web")),
            // yt-dlp's YouTube clients ("none" = yt-dlp's own choice). See Resolver.Args.
            S(c, "TUBE_YTDLP_CLIENTS", "default,-tv_samsung,-tv,-tv_simply") is var cl && cl == "none" ? "" : cl,
            // Optional yt-resolver sidecar: when set, audio comes from it and yt-dlp is not run in-process.
            NormalizeUrl(Get(c, "TUBE_RESOLVER_URL")),
            Opt(c, "TUBE_RESOLVER_TOKEN"),
            // Optional YouTube Music account: a Netscape cookies.txt, read only, reloaded when it changes.
            Opt(c, "TUBE_COOKIES"),
            // Sent as X-Resolver-Account so yt-resolver uses its own copy of the same cookies for audio.
            Opt(c, "TUBE_RESOLVER_ACCOUNT_TOKEN"));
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
