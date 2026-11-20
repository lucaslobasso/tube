namespace Tunebox.Server;

public sealed record Options(int Port, string YtDlp, string Lang, string Region, string ClientVersion, string WebDir, string YtDlpClients, string? ResolverUrl = null, string? ResolverToken = null)
{
    public const string Version = "0.1.0";

    public static Options From(IConfiguration c)
    {
        static string S(IConfiguration c, string key, string fallback)
        {
            var v = c[key];
            return string.IsNullOrWhiteSpace(v) ? fallback : v.Trim();
        }

        var portText = S(c, "TUNEBOX_PORT", "7336");
        if (!int.TryParse(portText, out var port) || port is < 1 or > 65535)
            throw new InvalidOperationException($"TUNEBOX_PORT must be a port number, got \"{portText}\".");

        return new Options(
            port,
            S(c, "TUNEBOX_YTDLP", "yt-dlp"),
            S(c, "TUNEBOX_LANG", "en"),
            // Empty means YouTube picks the region from the server's IP.
            S(c, "TUNEBOX_REGION", ""),
            S(c, "TUNEBOX_CLIENT_VERSION", "1.20251110.01.00"),
            S(c, "TUNEBOX_WEB", Path.Combine(AppContext.BaseDirectory, "web")),
            // yt-dlp's YouTube clients ("none" = yt-dlp's own choice). See Resolver.Args.
            S(c, "TUNEBOX_YTDLP_CLIENTS", "default,-tv_samsung,-tv,-tv_simply") is var cl && cl == "none" ? "" : cl,
            // Optional yt-resolver sidecar: when set, audio comes from it and yt-dlp is not run in-process.
            NormalizeUrl(c["TUNEBOX_RESOLVER_URL"]),
            string.IsNullOrWhiteSpace(c["TUNEBOX_RESOLVER_TOKEN"]) ? null : c["TUNEBOX_RESOLVER_TOKEN"]!.Trim());
    }

    static string? NormalizeUrl(string? v)
    {
        if (string.IsNullOrWhiteSpace(v)) return null;
        v = v.Trim().TrimEnd('/');
        if (!Uri.TryCreate(v, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
            throw new InvalidOperationException($"TUNEBOX_RESOLVER_URL must be an http(s) URL, got \"{v}\".");
        return v;
    }
}
