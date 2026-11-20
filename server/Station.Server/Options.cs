namespace Station.Server;

public sealed record Options(int Port, string YtDlp, string Lang, string Region, string ClientVersion, string WebDir, string YtDlpClients, string? ResolverUrl = null, string? ResolverToken = null)
{
    public const string Version = "0.1.0";

    public static Options From(IConfiguration c)
    {
        static string S(IConfiguration c, string key, string fallback)
        {
            var v = Get(c, key);
            return string.IsNullOrWhiteSpace(v) ? fallback : v.Trim();
        }

        var portText = S(c, "STATION_PORT", "7336");
        if (!int.TryParse(portText, out var port) || port is < 1 or > 65535)
            throw new InvalidOperationException($"STATION_PORT must be a port number, got \"{portText}\".");

        return new Options(
            port,
            S(c, "STATION_YTDLP", "yt-dlp"),
            S(c, "STATION_LANG", "en"),
            // Empty means YouTube picks the region from the server's IP.
            S(c, "STATION_REGION", ""),
            S(c, "STATION_CLIENT_VERSION", "1.20251110.01.00"),
            S(c, "STATION_WEB", Path.Combine(AppContext.BaseDirectory, "web")),
            // yt-dlp's YouTube clients ("none" = yt-dlp's own choice). See Resolver.Args.
            S(c, "STATION_YTDLP_CLIENTS", "default,-tv_samsung,-tv,-tv_simply") is var cl && cl == "none" ? "" : cl,
            // Optional yt-resolver sidecar: when set, audio comes from it and yt-dlp is not run in-process.
            NormalizeUrl(Get(c, "STATION_RESOLVER_URL")),
            S(c, "STATION_RESOLVER_TOKEN", "") is var tok && tok.Length > 0 ? tok : null);
    }

    // Deprecated: the app used to be called Tunebox. TUNEBOX_* is still read when the STATION_* variable is unset.
    static string? Get(IConfiguration c, string key) =>
        !string.IsNullOrWhiteSpace(c[key]) ? c[key] : c["TUNEBOX_" + key["STATION_".Length..]];

    static string? NormalizeUrl(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return null;
        v = v.Trim().TrimEnd('/');
        if (!Uri.TryCreate(v, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
            throw new InvalidOperationException($"STATION_RESOLVER_URL must be an http(s) URL, got \"{v}\".");
        return v;
    }
}
