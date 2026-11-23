using System.Net;
using System.Text.Json;

namespace Tube.Server;

/// <summary>
/// Audio through a shared yt-resolver sidecar (TUBE_RESOLVER_URL) instead of an in-process
/// yt-dlp. The sidecar resolves, caches, re-resolves expired URLs and proxies the bytes in chunks;
/// this class warms it and passes the player's request through.
/// </summary>
public sealed class RemoteResolver
{
    readonly HttpClient http;
    readonly string token;
    readonly string accountToken;
    readonly Account? account;
    (DateTimeOffset At, bool Value) info;

    /// <param name="accountToken">TUBE_RESOLVER_ACCOUNT_TOKEN: sent as X-Resolver-Account while signed in, so the
    /// sidecar resolves with its copy of the account's cookies (Premium, age-restricted).</param>
    public RemoteResolver(string baseUrl, string? token, string? accountToken = null, Account? account = null)
    {
        this.token = token ?? "";
        this.accountToken = accountToken ?? "";
        this.account = account;
        http = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(10),
        })
        { BaseAddress = new Uri(baseUrl + "/"), Timeout = Timeout.InfiniteTimeSpan };
    }

    HttpRequestMessage Request(HttpMethod method, string path)
    {
        var req = new HttpRequestMessage(method, path);
        if (token.Length > 0) req.Headers.TryAddWithoutValidation("X-Resolver-Token", token);
        if (UseAccount) req.Headers.TryAddWithoutValidation("X-Resolver-Account", accountToken);
        return req;
    }

    /// <summary>Whether requests carry X-Resolver-Account: an account token is configured and the account is signed in.</summary>
    internal bool UseAccount => accountToken.Length > 0 && account is { SignedIn: true };

    internal HttpRequestMessage RequestFor(string path) => Request(HttpMethod.Get, path);

    /// <summary>Warms the sidecar's cache for a track. Failures are ignored; play will report them.</summary>
    public void Prepare(string id, bool low = false) => _ = Warm(id, low);

    /// <summary>The query string for the sidecar: audio, plus the low-bitrate selector when asked.</summary>
    internal static string Query(bool low) => low ? "?kind=audio&q=low" : "?kind=audio";

    async Task Warm(string id, bool low)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            using var req = Request(HttpMethod.Get, $"resolve/{id}{Query(low)}");
            using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        }
        catch (Exception) { /* best effort */ }
    }

    /// <summary>Whether the sidecar can run yt-dlp (its /info "ytdlp" is not null). Cached for 30 s.</summary>
    public async Task<bool> Extractor(CancellationToken ct)
    {
        if (DateTimeOffset.UtcNow - info.At < TimeSpan.FromSeconds(30)) return info.Value;
        var ok = false;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(3));
            using var req = Request(HttpMethod.Get, "info");
            using var res = await http.SendAsync(req, cts.Token);
            if (res.IsSuccessStatusCode)
            {
                using var doc = await JsonDocument.ParseAsync(await res.Content.ReadAsStreamAsync(cts.Token), cancellationToken: cts.Token);
                ok = doc.RootElement.TryGetProperty("ytdlp", out var y) && y.ValueKind == JsonValueKind.String;
            }
        }
        catch (Exception) when (!ct.IsCancellationRequested) { }
        info = (DateTimeOffset.UtcNow, ok);
        return ok;
    }

    static readonly string[] Forwarded = ["Range", "If-Range"];

    public async Task Proxy(HttpContext ctx, string id, bool low = false)
    {
        using var req = Request(new HttpMethod(ctx.Request.Method), $"stream/{id}{Query(low)}");
        foreach (var name in Forwarded)
            if (ctx.Request.Headers.TryGetValue(name, out var v)) req.Headers.TryAddWithoutValidation(name, v.ToString());

        using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ctx.RequestAborted);
        if (res.StatusCode == HttpStatusCode.Unauthorized) throw new ResolveException("yt-resolver refused the token (TUBE_RESOLVER_TOKEN)");
        if (res.StatusCode >= HttpStatusCode.InternalServerError || res.StatusCode == HttpStatusCode.BadRequest)
            throw new ResolveException($"yt-resolver answered {(int)res.StatusCode}");

        ctx.Response.StatusCode = (int)res.StatusCode;
        var h = ctx.Response.Headers;
        h.AcceptRanges = res.Headers.AcceptRanges.Count > 0 ? string.Join(", ", res.Headers.AcceptRanges) : "bytes";
        if (res.Content.Headers.ContentType is { } ct) ctx.Response.ContentType = ct.ToString();
        if (res.Content.Headers.ContentLength is long len) ctx.Response.ContentLength = len;
        if (res.Content.Headers.ContentRange is { } cr) h.ContentRange = cr.ToString();
        if (res.StatusCode is HttpStatusCode.OK or HttpStatusCode.PartialContent) h.CacheControl = "private, max-age=3600";

        if (HttpMethods.IsHead(ctx.Request.Method)) return;
        await using var body = await res.Content.ReadAsStreamAsync(ctx.RequestAborted);
        await body.CopyToAsync(ctx.Response.Body, 64 * 1024, ctx.RequestAborted);
    }
}
